using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ECommerce.Service.Dtos.BlogDtos
{
    public class BlogPostImageDto
    {
        public int Id { get; set; }     // BlogPostImage ID
        public int ImageId { get; set; }
        public int SortOrder { get; set; }
        public string Url { get; set; } // Görsel URL
    }

}
